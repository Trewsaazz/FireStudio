create table items (id integer not null primary key, name varchar(30) not null, price numeric(9,2), qty integer default 0, category varchar(10))
--#
create table log (seq integer, msg varchar(200))
--#
create table audit (id integer, action varchar(10), old_value varchar(50), new_value varchar(50))
--#
create domain d_money as numeric(18,2)
--#
create exception e_negative 'Negative value'
--#
create exception e_fmt 'Bad value @1 in @2'
--#
create sequence seq_a
--#
create sequence seq_b
--#
insert into items values (1, 'Widget', 9.99, 10, 'A')
--#
insert into items values (2, 'Gadget', 19.50, 5, 'A')
--#
insert into items values (3, 'Doohickey', 4.25, 0, 'B')
--#
insert into items values (4, 'Gizmo', 99.00, 2, 'B')
--#
insert into items values (5, 'Thingamajig', 0.75, 100, 'C')
--#
create procedure helper_double (x integer) returns (y integer)
as
begin
  y = x * 2;
  suspend;
end
--#
create procedure helper_exec (x integer) returns (y integer)
as
begin
  y = x + 100;
end
--#
create procedure helper_rows (n integer) returns (i integer)
as
begin
  i = 1;
  while (i <= n) do
  begin
    suspend;
    i = i + 1;
  end
end
