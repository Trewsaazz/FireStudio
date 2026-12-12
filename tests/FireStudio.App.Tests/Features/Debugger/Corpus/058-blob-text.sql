-- run: select * from blob_demo
create procedure blob_demo returns (b blob sub_type text, n integer)
as
declare variable acc blob sub_type text;
declare variable i integer = 0;
begin
  acc = '';
  while (i < 5) do
  begin
    i = i + 1;
    acc = acc || 'row ' || i || ';';
  end
  b = acc;
  n = char_length(acc);
  suspend;
end
